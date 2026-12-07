-- M09: interns are an employment type of their own (audience rules such as "everyone except interns").
ALTER TABLE iam."user" DROP CONSTRAINT user_employment_type_check;
ALTER TABLE iam."user" ADD CONSTRAINT user_employment_type_check CHECK (employment_type IN ('employee', 'contractor', 'intern', 'external'));
